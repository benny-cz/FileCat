# CAB Quantum decoding is removed from FileCat's scope

*Decision record for plan §10.2, OQ-1. It closes the question that `QUANTUM_SOURCE_RESEARCH_20261128.md` left open.*

## The owner's decision

On 1 December 2026 the owner answered OQ-1: "I do not have any better sources, you do the research and adjust
youself. if quantum compression method cannot be done even after deeper research, drop it". The plan had kept WP-Q1,
WP-Q2 and gate G-QTM Blocked because only an explicit change of scope could remove a required feature (plan §10.2);
this answer is that change, conditional on a further search.

## The further search (1 December 2026)

The search looked for anything the 28–30 November audit had not settled: a patent, a licence statement on the one
known description, and new publications from the two open leads.

| Lead | Result |
|---|---|
| A patent on Quantum (David Stafford, Cinematronics) | Searches of patent records found none. A patent would describe the method, not the CAB-specific models, tables and framing that `SOURCES.md` §5 requires an admissible origin for |
| [S-QTM, Russotto's article](http://www.russotto.net/quantumcomp.html) | The host refused connections. The registered, hashed copy states no licence (`SOURCES.md` §5); nothing new can change that finding |
| [exav](https://github.com/sylvinus/exav) (MIT) | The current default branch still names no document for the "functional specification" its decoder claims, and publishes no generator, inputs or expected hashes for Quantum; the decoder file holds unit tests only |
| [rosetta](https://git.bug.tools/bug/rosetta) | The repository states that no licence has been chosen; its notice file has no Quantum provenance entry, and its CAB tests publish no Quantum vectors with expected output hashes |
| Independent permissive decoders | None found. The known decoders are LGPL (libmspack, 7-Zip, Wine) or name those as their source (the 28–30 November audit); a pure-Go CAB reader refuses Quantum by name |

Two further facts close the remaining route. The CAB-specific rules (models, selectors, tables, interval arithmetic,
framing) have no written origin apart from S-QTM and the excluded implementations, so route 2 of `SOURCES.md` §5 has
nothing to start from. And FileCat's implementer is a language model whose training may include the public LGPL
decoders, so it cannot certify a clean-room derivation of those rules, whether from black-box probes of Windows' FDI or
otherwise. Neither route of `SOURCES.md` §5 can be met.

## What changes

Following the owner's instruction, Quantum decoding is removed:

- **Scope.** WP-Q1, WP-Q2 and G-QTM are removed (plan §8.3, §7.5, §9); OD-8 no longer includes Quantum; DF-1 reads "no
  Quantum reading or writing"; OQ-1 is answered and OQ-6 is moot. The ledger rows are marked Removed.
- **Behaviour.** Unchanged from what every build so far has done: a Quantum CAB folder is listed, opening one of its
  files fails with CAB-E-QTM-NONE, Test reports those files not checked (CAB-T-05), and a cabinet with a Quantum CAB
  folder is read-only (CAB-RO-18).
- **Code.** The switch `CabFormat.QuantumDecoderPresent` and its decoder-present branches are gone. The planner's
  CAB-OP-07 refusal, which a Quantum source could not reach (its features are refused first), became an invalid-source
  guard, and its text was removed. No code derives from S-QTM.
- **Specification.** `CODECS.md` §6 (the quarantined design, its vectors and the test-only encoder) is deleted.
  `UI_TEXT.md` drops CAB-OP-07, CAB-E-QTM-MATCH, CAB-E-QTM-SHORT and CAB-REL-01q, and CAB-REL-01r now says Quantum
  cabinets are "listed but not extracted" (also in the 1.1.0 release notes). `TESTS.md` §2.10, §2.11, §3.4, the
  Quantum fuzz family and the Quantum-only rows are removed; the refusal tests stay. `EXPERIMENTS.md` EX10, EX12-5 and
  EX15 remain as historical records. `SOURCES.md` §5 records the decision.
- **Kept on purpose.** The fuzz runner's timeout table still lists the two Quantum target names, which no harness
  registers, so that the runner of the running source-074 campaign stays byte-identical. The bit reader keeps its bytes
  mode, so the inputs of the LZX gates do not change.

A later version could add Quantum only with a new source record that meets `SOURCES.md` §5 and a new plan revision.
