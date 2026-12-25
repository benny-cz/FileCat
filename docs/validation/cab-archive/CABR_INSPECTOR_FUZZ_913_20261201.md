# Source-913 CAB inspector fuzz seal

The Ubuntu `linux-x64` `cab-inspector` target completed at source
`9139963aafb1d02eb913b4e3a4c66b12f89d7228`. Its raw transport remains in
the worktree's ignored `.tmp/storage-evidence/ubuntu/` store at SHA-256
`fcf1fcd9eb4204ab6bb2c4ee2d436d37c3c8dad772bcdb836f450a2fd6743ffc`.
The [transport sidecar](runs/G-READ-cab-inspector-fuzz-913-20261201/transport.tar.json)
has SHA-256 `c27929bf4b55e02f9743ee8de82bf0d3f68652a1ad12bd191cc05ff20965071f`.
The independent [host verification](runs/G-READ-cab-inspector-fuzz-913-20261201/verification.json)
has SHA-256 `3c2e8737f3985b7e2ee8b7f083fec756c9ca6c1556aca47ad4a2aac1c6ec288b`.
It checked the source image, canary, short trial, expected production methods,
terminal report and 18 seeds. It accepted **9,394.638 CPU-seconds** (2.610
CPU-hours) and **38,608,663 calls**, with zero artifacts and zero skipped
oracles. The target exceeds its two-hour floor.

The extra byte-parity [receipt](runs/G-READ-cab-inspector-fuzz-913-20261201/seed-parity.json),
SHA-256 `1cb89d4989174247dc7b39a5f6e3ca3e7f17f90a762021b2f97f99944d793095`,
finds that the 17 deterministic seeds match an independently generated
Windows archive byte for byte. Only `signed.bin` differs because
`CabSignedFixture` generates a new RSA key and certificate per process. The
target-specific [semantic receipt](runs/G-READ-cab-inspector-fuzz-913-20261201/seed-semantics.json),
SHA-256 `33eeb7ee996cef6f9bbd65a13c33167c065fe4d477f0cc588670a14855e03ec9`,
checks both signed cabinets' bounded signature areas, DER lengths, CAB body
digests and length links. After normalizing only the signature offset and
length fields, both CAB bodies have SHA-256
`e2980c6dae0c8c8fbb9fbff47fd35f0c700422a34f47d529991a8fa742d6177b`.
A deliberately changed CAB body was rejected. The signed seed is therefore
semantically equivalent for this target while its signature bytes remain
distinct.

The CAB read family seal, cross-platform final-corpus replay and independent
source-input review remain open.
