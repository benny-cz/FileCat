# Source-913 CAB trust fuzz seal and cross-platform replay

The authorized Ubuntu x64 `cab-trust-answer-long-913-2` run ended naturally on
30 November 2026 at candidate `9139963aafb1d02eb913b4e3a4c66b12f89d7228`
(tree `c3a0c3d3279289d73dec3f9a4b7046cc6042a69b`). Its sealed transport
is retained in this worktree's ignored `.tmp/storage-evidence/ubuntu/` as
`cab-fuzz-913-cab-trust-answer-long-913-2-evidence.tar.gz` (5,968,288 bytes,
SHA-256 `fe9f38116d0046ee1f0ae3d874171dcdf8b62af0c4a712d172304595704f6b73`).
The [sidecar](runs/WP-S1-trust-fuzz-913-20261130/transport.tar.json),
[independent transport verification](runs/WP-S1-trust-fuzz-913-20261130/verification.json)
and [campaign check](runs/WP-S1-trust-fuzz-913-20261130/campaign-verification.json)
bind the clean image, intentional canary and replay, short trial, 27 synthetic
seeds, 14 production methods, exit 0, no artifacts and no oracle skips. The
run used **8,769.476262 CPU seconds** (2.436 hours) over 167,142,618
executions, above the two-hour signature target and family floor. The
[seed-parity check](runs/WP-S1-trust-fuzz-913-20261130/seed-parity.json)
matched all 27 image seeds byte for byte to the retained source-generated
archive, SHA-256 `09190c0324a201829b1a3fe9f56e9fbab796b1f08f162083c8d535639cc7627d`.

The sealed final corpus contained 119 inputs (6,070 bytes, aggregate SHA-256
`B8AF198BFFCB30964F1FDE2417D8DCE4EDB66F5B79A9F27733BBBF7289248F6D`).
The [Windows replay](runs/WP-S1-trust-fuzz-913-20261130/win-final-corpus-replay.json)
and [Apple Silicon replay](runs/WP-S1-trust-fuzz-913-20261130/mac-final-corpus-replay.json)
each read all 119, accepted 47, refused 72 and found zero failures. Both used
the same source-913 packet as their independently built structured harnesses.

**Input-equivalence audit.** From source 913 to the branch at
`edd02b6900c131f95258c2ec28589895f75276b4`, Git shows no change under
`src/FileCat.Core/Inspect`, `src/FileCat.Archives`, or
`eng/validation/archive-writing/ArchiveFuzzHarness/CabSignatureTargets.cs`.
The production Core changes are in `ArchiveCabTransformPlan`, the command
registry and key parser, local file enumeration, and listing filtering. The
only compiled fixture-helper change adds a default-false optional parameter
to `MsiTestTableWriter`. The trust target calls `SignatureTrustAnswer` and
`CabInspector.TrustStatus`; its verified production-method report contains
only those Inspect methods. These intervening changes do not enter its
generator, grammar, status oracle or seed bytes. The source-105 Windows
structured lane and source-573 Mac continuation also have unchanged Inspect
and trust-target code through source 913. This is a method-level audit of
`CABS-fuzz`, not a blanket equivalence claim for other CAB targets.

After the local merge of `origin/main` at
`11d170dd43282e9edadeabbd2f1dd54b995b9fa2`, the same path audit still
shows no changes to Inspect, the CAB archive reader, Archives, or the trust
target. The newly merged Core `StateModels.cs` edit changes only the comment
on the theme setting. It is not called by this target. This preserves the
trust input-equivalence conclusion through that merge.

The Windows 27-seed structured lane passed 4.293 CPU-hours. Two distinct
Apple Silicon 27-seed passes passed 4.428 CPU-hours in total, with the same
seed names and hashes as the source-913 sealed transport. The supplementary
pass and its [combined verification](CABS_STRUCTURED_MAC_913_20261130.md)
complete `G-SIG (c)`. The earlier 26-seed Mac pass is retained but is not
credited to this floor. Independent review remains `G-SIG (d)`.
