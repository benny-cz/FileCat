# Source-913 CAB signature parser fuzz seal

The Ubuntu `linux-x64` `authenticode-signature` target completed at source
`9139963aafb1d02eb913b4e3a4c66b12f89d7228`. Its raw transport is retained
in the worktree's ignored `.tmp/storage-evidence/ubuntu/` store at SHA-256
`3b70bd4f484908eabd4a1b175183c8dd1d0247c656a6922a61528e673a3f3033`.
The [transport sidecar](runs/G-READ-authenticode-signature-fuzz-913-20261201/transport.tar.json)
has SHA-256 `b725fed7e0c96a7f29d7c7c3ee1edf81c7b98185013f8dade2c748b2b12a12f0`.
The independent [host verification](runs/G-READ-authenticode-signature-fuzz-913-20261201/verification.json)
has SHA-256 `84e3267977c87f348a1a92c5780df2e388b32ee63d4b66df9bce0cfdf5613b1a`.
It reopened the sealed image, canary, short trial and run, checked the expected
production methods and terminal state, and accepted **9,440.650 CPU-seconds**
(2.622 CPU-hours) and **60,609,312 calls** with zero artifacts and zero skipped
oracles. The target exceeds its two-hour floor.

The extra byte-parity comparison against the independently generated Windows
[seed archive](runs/G-READ-structured-win-913-20261130/seeds.tar.gz) reported
three changed seeds in its [receipt](runs/G-READ-authenticode-signature-fuzz-913-20261201/seed-parity.json),
SHA-256 `4c3c8673d99e3007668181b9b6311ab1cbcf59dbc1ea8d24eb8d50a02c4874fb`.
`CabSignedFixture` creates a fresh RSA key and time-bounded certificate in each
process; therefore the three signed seeds cannot have identical bytes across
independent generators. The unsigned and ASN seeds match byte for byte.

The target-specific [semantic receipt](runs/G-READ-authenticode-signature-fuzz-913-20261201/seed-semantics.json),
SHA-256 `92963fa92dcc2e1ea1ac6b55d65bffd2d889cc621db5eda0c95502c062691bde`,
checks both signed CABs' bounded signature areas, DER lengths, CAB body digests,
length links and exact relationships to their two blob seeds. It normalizes
only the eight-byte signature offset/length fields and compares the remaining
CAB body, SHA-256 `e2980c6dae0c8c8fbb9fbff47fd35f0c700422a34f47d529991a8fa742d6177b`.
The signatures differ, while the body and deterministic seeds match. The
checker also refused deliberately altered CAB body and blob bytes in two
negative probes. This semantic check is confined to this signed-seed target;
the other CAB read targets retain exact byte parity.

This source-913 run preceded a coverage correction: its mode 2 sent the raw
signed blob directly to `AuthenticodeSignature.Read`, while `TESTS.md` §6.2
requires the bytes to form a PE certificate table and pass through
`PeInspector.ReadSignature`. The later harness now wraps the mutated table in a
bounded PE image, seeds two certificate entries, and checks that both were
parsed. The corrected target needs a new two-hour run; the source-913 transport
remains historical evidence for the CAB blob and cabinet modes. The CAB read
family seal, cross-platform final-corpus replay and independent source-input
review remain open.
