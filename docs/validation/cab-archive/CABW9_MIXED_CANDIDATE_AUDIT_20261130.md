# CAB write fuzz runs across pinned candidates

The [three-run declaration](runs/WP-W9-mixed-current-20261130/listing.json),
SHA-256 `82e237967907ecfc30ee8356010724338fb9d420f67afb2ef8df51e0b4691c17`,
compares sealed Ubuntu fuzz transports with the local integration candidate
`e38c1c50e87c4cbce938accefa49ef4173c0af7b`. It is an interim
target-specific input-equivalence audit, not a CAB write family seal.

`verify_fuzz_candidate_transport.py campaign-mixed` independently reopened
the strict-catalog transport from `17e6440816a9e3a4148b3992008003341c7c3392`
and the LZX and MSZIP round-trip transports from
`9139963aafb1d02eb913b4e3a4c66b12f89d7228`. Each passed the existing
candidate-bound transport check. The mixed verifier compared the full Git
path diff, selected the source, harness, linked fixture and build files that
form the fuzz image, and checked both Git blob IDs for every declared changed
input. It rejected an empty or wrong declaration in its regression tests.

The declaration records 12 changed build inputs after the strict-catalog
run and seven after each round-trip run. The strict target does not call the
changed encoder, CAB planner or embedded-MSI routines. Both round-trip
targets do not call the changed CAB planner. The other changes are the merged
main branch's command, hidden-item, listing and theme-setting code. These
are **proposed equivalence judgments**: the verifier proves their exact
identity and completeness, but an independent implementation review must
confirm the target call graphs before a gate can reuse the hours.

The verified runs total **9.926 CPU-hours** in the CAB write family:
strict catalog 3.083, MSZIP round-trip 2.978 and LZX round-trip 3.865.
`cab-plan-assessment` and `cab-writer` still have no sealed hours in this
audit. The family remains below 24 hours, and `frame-guard` is 236 of the
required 1,000. Other writer reach conditions also await the active
planner/writer runs. `G-WRITE (a)` stays Planned. The run transports remain
in this isolated worktree's ignored `.tmp/storage-evidence/ubuntu` folder;
the individual committed receipts carry their hashes.

Reproduce the partial report from the worktree root with:

```text
python eng/validation/archive-writing/verify_fuzz_candidate_transport.py campaign-mixed e38c1c50e87c4cbce938accefa49ef4173c0af7b docs/validation/cab-archive/runs/WP-W9-mixed-current-20261130/listing.json cab-strict-catalog
```

The command checks the whole CAB write family's target and reach floors even
when one target is named to select that family. A later final-candidate
packet must include the remaining sealed runs and repeat the exact diff and
blob audit against that candidate.
