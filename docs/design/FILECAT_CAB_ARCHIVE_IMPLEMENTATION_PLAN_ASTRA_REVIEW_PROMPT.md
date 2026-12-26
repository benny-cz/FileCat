# Astra: independent review of the FileCat CAB implementation plan

You are Astra, independently reviewing Fable's CAB implementation plan in the FileCat Git repository. Review the
design and correct substantive defects in its documents. Do not implement CAB. Be rigorous about correctness,
security, provenance and usability; judge findings by their consequences, not their number. A section that is
already correct needs no change.

The owner wants an implementation-ready specification: the implementer should build, test and record evidence,
without choosing missing designs, researching formats or searching for integration points. Determine whether this
particular plan meets that standard. Its length, precision and previous review history are not evidence that it does.

## 1. Establish the actual review baseline

Work from the current Git checkout and its applicable instructions. Record the branch or detached state, full HEAD
commit and relevant uncommitted changes. Preserve other work. Do not switch revisions or discard changes to make
the checkout match the plan. Distinguish committed code, working-tree changes and proposed additions.

Read the complete specification package:

- `docs/design/FILECAT_CAB_ARCHIVE_IMPLEMENTATION_PLAN.md`
- `docs/design/cab/FORMAT.md`
- `docs/design/cab/CODECS.md`
- `docs/design/cab/EMBEDDED_AND_SIGNATURES.md`
- `docs/design/cab/UI_TEXT.md`
- `docs/design/cab/TESTS.md`
- `docs/design/cab/EXPERIMENTS.md`
- `docs/design/cab/SOURCES.md`

On the first pass, read the main plan through §10 and the seven appendices; read §11 after forming your initial
findings, as §3 below requires.

The seven appendices are normative, not optional background. Locate renamed files in Git when necessary and record
the actual paths. If something is missing, review the available material, identify the affected scope and withhold a
complete readiness verdict for it; do not invent an appendix's contents or silently substitute the main plan.

Read the governing requirements in `docs/design/FILECAT_CAB_ARCHIVE_PLANNING_PROMPT.md`, the relevant sections of
`docs/design/FILECAT_ARCHIVE_WRITE_IMPLEMENTATION_PLAN.md`, ADR-01, ADR-06, ADR-07 and `THIRD-PARTY-NOTICES.md`.
Inspect the current archive-writing route decision, remaining-work and qualification records, the applicable test
instructions, CI and release validation. Find these in the repository; a previous review's missing-file report is
not evidence that a file is still absent.

Verify the main plan's §2.4 integration claims against the current code, including its claims of unchanged behavior.
Use paths and symbols; moved line numbers are not defects. An explicitly proposed new symbol is not missing design
merely because it has not been implemented. Check that its definition and supplying work package are specified.
Treat the plan's historical commit comparisons as claims to verify, not as the current baseline.

Begin the report with what you actually inspected, the reviewed revision, available tools and platforms, and any
missing evidence. Do not present a recorded experiment or test result as one you personally reproduced.

## 2. Preserve decisions and source boundaries

Keep the eight settled owner decisions: a FileCat-owned MIT LZX encoder in the first writing release; best-level
output at least as small as `makecab` at the same window; explicit danger-styled consent before changing a signed
cabinet, producing an unsigned result; multi-cabinet reading with single-cabinet writing; warning and confirmation
for omitted empty directories; preserving Windows read-only, hidden, system and archive attributes on Pack; a
release after 1.0; and Quantum decoding, signature details and cabinets inside EXE/MSI files in scope.

Check the planning prompt for their exact conditions. Distinguish those decisions from Fable's defaults, extensions
and proposed alternatives. Challenge an unsound default with evidence. Do not silently relax a requirement or treat
an unanswered owner question as an approval. A safe unsupported state is not completion of a required feature.

Apply the project's licensing and provenance rules to review research as well as proposed code. Do not open,
search within, copy, translate or derive algorithms from the implementation code of libmspack, cabextract, Wine,
ReactOS, 7-Zip, p7zip, gcab, msitools, libmsi, libgsf, chmlib, Ms-Compress, wimlib, osslsigncode, XADMaster or
compcol. Exclude `src/FileCat.Archives.Rar15/` and `tests/FileCat.Core.Tests/Rar15TestEncoder.cs` from code searches.
Their license files and documentation may be checked. Constrain web searches to permitted sources to avoid
unnecessary exposure to excluded implementation snippets. Test tools may serve as black-box oracles, not sources
of implementation knowledge. Do not introduce a clean-room route involving excluded code.

Use primary specifications, Microsoft documentation and SDK headers, permitted pinned sources with verified terms
and provenance, and reproducible black-box evidence. A permissive label alone does not establish source lineage.
Keep documentation-derived implementations distinct from copying code printed in a document. Use `SOURCES.md` as
the source register to audit, not as proof that every entry is admissible. Any newly relied-on source must pass the
same checks and be recorded there.

## 3. Review independently, then reconcile

Form your initial findings before reading the main plan's §11 review dispositions or earlier review reports.
Afterwards use those records to check whether a concern is already resolved in the actual normative text. Do not
accept a disposition merely because it says "resolved", and do not repeat an old finding whose fix is adequate.

Where independent subagents are available, give separate owners the format/codecs, security/provenance,
repository/contracts, UX and validation/release angles. Each should form its findings before synthesis and see the
relevant specification and code, not a prescribed conclusion. Coordinate within available concurrency. You own
the cross-document consistency check and implementer dry run. If working alone, keep those passes separate.

The following are review targets, not assertions that the plan is wrong.

### A. Format and codec correctness

Check the complete CAB, MSZIP, LZX and Quantum specifications, algorithms, tables, constants and worked vectors
against permitted evidence. Recompute consequential arithmetic and examples rather than trusting internally
consistent prose. Distinguish format rules, Windows implementation limits, observed behavior and FileCat policy.

Trace physical `CFDATA` records, split compressed blocks, checksums, folder continuity and per-cabinet versus set
limits through `FORMAT.md`, `CODECS.md`, the main contracts and tests. Check malformed and legitimate edge cases,
including empty files/folders, partial data and damage that does not coincide with a member boundary.

Dry-run the LZX encoder: match selection, repeat-offset state, code lengths, bit emission, frame boundaries, E8
translation, stored fallback, window limits and resource bounds. Verify that every allowed tuning configuration
remains valid and that the parameter search is specified work, not algorithm research left to implementation.

Audit the frozen corpus, reproducible inputs, pinned reference tools and fair `makecab` comparisons: identical
bytes, ordering, folder layout and relevant container settings; each window independently; payload and cabinet
sizes distinguished. Prototype results and round trips through FileCat's own decoder do not prove the quality or
interoperability gates. Do not weaken OD-1 or OD-2 if the target remains unproven.

### B. Security, provenance and embedded containers

For the Quantum issue in OQ-1 and `SOURCES.md`, establish exactly which prose, tables and code influenced the
specification and what permission or permitted independent evidence supports their use. Owner consent alone does
not establish a grant from a third-party rightsholder. Keep unresolved provenance blocked; do not relabel it as an
ordinary qualification gate or remove required Quantum support without an explicit scope decision.

Check PE, compound-file and MSI parsing, stream names, table/string encodings, cabinet discovery and external
cabinet references. Trace bounded parsing and safe sibling resolution through the file actually opened: regular
files, links/reparse points, case ambiguity, traversal, races, rediscovery and aggregate set/host limits. Verify
that embedded and nested cabinets remain read-only through every capability and mutation entry point.

Trace signature detection, digest coverage, displayed signer details and native trust verification separately.
Prove the relationship between the inspected bytes and the file Windows checks; review helper isolation, hostile
answers, offline behavior, handle lifetime, cancellation and timeout. No state or wording should claim more than
the evidence establishes. Include regressions from extracting the shared PE signature parser.

### C. Repository integration and transactional safety

Trace the full path from capture and assessment through planning, review grants, worker requests, fresh verification,
publication, recovery and source removal. Check the manifest, metadata digests, raw-folder witnesses, encoded-folder
rules and retained snapshots together. The parent must validate hostile worker output; a second use of the same
buggy algorithm is not independent proof of preservation.

Audit every shared contract change, not only the two emphasized worker changes: enums, profile slots, wire schemas,
generations and records, nullable attributes, persisted sessions, listing notes, capability/refusal caches, Test
dispatch and no-follow file access. Trace actual producers and consumers, old/new failure behavior, linked-source
assembly boundaries and regression coverage for the existing formats.

Follow every mutation entry point, especially F6, F4, rename, delete and Pack into an existing cabinet. Check that
signature-removal consent is bound to the reviewed baseline, and that cancellation, conflicts, queues and no-op
jobs neither bypass nor spuriously demand it. Distinguish saving an edited member separately from rewriting its
cabinet by inspecting the actual Save copy path.

For omitted directories, follow `OmittedDirectoryIds` and committed-input identities through conflict resolution,
consent, publication, ancestor retention, source deletion and result counts. Cover mixed selections, all-omitted
selections, existing archive descendants and failed publication. For attributes, follow the opened source through
capture, digest, wire and output, including the distinction between ordinary replacement and an owned edit copy.

Recalculate the consequential output, memory, source-I/O, CPU and aggregate budget formulas. Check that their
assumptions match real stream access, repeated solid-folder reads, cancellation and worker ceilings.

### D. UX and cross-platform behavior

Compare `UI_TEXT.md` with the operation tables, reason catalog, code conventions and tests. Review truthful Test
results, incomplete versus empty sets, unsupported codecs, read-only explanations, name encoding, hostile name
escaping, Details columns, vanished archive folders and post-job summaries. Check the practical consequences of
the fixed name-encoding default and its alternative without deciding an owner preference by assumption.

Verify consistent keyboard navigation, focus and safe defaults, accessibility, existing theme resources and danger
styling, contrast, scaling, long/localized text and constrained layouts. Specify fixes using FileCat's existing UI
patterns. Check Windows, Linux and macOS differences and that advisory notes cannot change authorization or make a
complete listing appear incomplete. Do not redesign unrelated UI.

### E. Tests, evidence and delivery feasibility

Trace requirements to tests and inspect what each test actually asserts. Look for circular reader/writer oracles,
unreachable fixtures, self-confirming constants, inconsistent vectors and acceptance claims without an executable
check. Verify fixture ownership and provenance, meaningful valid-input fuzz reach, malformed-input coverage,
cancellation and shared-format requalification. Evaluate OQ-6's alternatives against the evidence they would retain.

Audit the work-package dependency graph and buildable intermediate states, independent extras, branch ancestry,
CI filters and actual gate enforcement. Check whether shared definitions or tests arrive before their consumers.
Trace evidence validity through fixes, merges, release candidates and final route publication: qualification must
cover the code shipped, with affected checks repeated, without an impossible evidence/merge cycle or blanket reruns.
Preserve the owner's route approval and existing 1.0 records; verify the post-1.0 release-validator design.

Use small, isolated calculations or probes when they settle a concrete uncertainty. Follow repository test and
machine instructions, run unelevated, avoid personal files and certificate-store changes, and keep owned probes
separate from product code. Do not run long fuzz campaigns or full release qualification merely to review a plan.
Record unavailable platforms and unexecuted checks honestly; they are not automatically missing design.

## 4. Perform an implementer dry run

Across the passes, trace representative complete scenarios: ordinary creation with each writing method; a mixed
raw/re-encoded-folder update; an F6 move with omitted directories; a signed F4 commit; a set with continuation and a
missing or replaced neighbor; an embedded MSI cabinet; and Quantum with and without a qualified decoder.

For each, can an implementer identify all inputs, contracts, algorithms, error outcomes, integration changes and
independent acceptance evidence without inventing anything? Follow cross-references until they end in actual
definitions. Check that terms, IDs, byte layouts, vectors, strings, work packages and test expectations agree across
the documents. A fully specified check may remain unrun; missing source, algorithm or design cannot hide behind a
gate. State readiness per stage and affected package, separately from release qualification and owner approvals.

## 5. Correct demonstrated defects and finish

For each accepted finding, record an ID, severity, exact document section or quoted clause, concrete failure
scenario, evidence, affected packages and the smallest complete correction. Use **Blocker** for a design that is
wrong, unsafe, provenance-blocked or requires unspecified design/research; **Major** for a consequential integration,
validation or usability gap likely to cause rework; **Minor** for bounded clarity. Separate verified facts,
inferences and recommendations. Give repository path/symbol/line references and exact primary-source URLs for
external claims. A failed fetch does not establish that a claim is false.

Apply evidence-backed corrections directly to the main plan and affected appendices. Update all dependent rules,
vectors, strings, test specifications, package dependencies, readiness claims and launcher instructions that the correction
actually changes. Preserve stable IDs and sound design; avoid cosmetic rewriting or generic checklist growth.
Do not modify production or test code, CI or release approvals. Preserve historical measurements; correct a mistaken
interpretation with an explicit erratum. Label new review evidence as such. Do not commit, push or merge as part of
this review.

When a complete correction cannot be established from permitted evidence, state the unresolved dependency and its
effect on readiness. Do not fill it with speculation or defer a hidden design choice to the implementer. Distinguish
an owner policy choice from missing technical evidence or third-party permission. Ask only questions that materially
block a decision; give the recommended default, why it is appropriate and precisely what depends on the answer.

Write `docs/design/FILECAT_CAB_ARCHIVE_ASTRA_REVIEW.md` with:

1. Inspection scope, actual Git baseline and evidence limits.
2. Verdict before and after corrections, with readiness by stage/package and any remaining dependencies.
3. Severity-ordered findings, their evidence, corrections and final dispositions.
4. Material rejected concerns, briefly explaining why the existing design is sufficient.
5. Changed files, checks actually performed, unresolved owner questions and the safe next implementation step.

Perform one follow-up limited to verifying accepted fixes, their direct consequences and cross-document consistency.
Resolve direct regressions within that pass; if one remains, report its effect on readiness. Do not restart broad
reviews, invent a finding quota or repeat qualification that the review did not invalidate. Once concrete findings
are resolved or explicitly blocked, finish. A justified "no further change needed" is a successful outcome.
