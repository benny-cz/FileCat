# Current CAB trust structured mutation on Apple Silicon

> The linked packet is a role-redacted retained copy. Source transfer checks used the
> original packet; its hash and the retained hash are mapped in the
> [redaction record](EVIDENCE_ROLE_REDACTION_20261201.md).

The authorized `osx-arm64` machine completed a supplementary
`cab-trust-answer` pass from source packet SHA-256
`1beec96ae868bb2281d769320f69fd6c3f87b11e214047b4a0498051ebc6377f`,
byte-identical to `git archive --format=tar.gz` of
`9139963aafb1d02eb913b4e3a4c66b12f89d7228`. Its final report has
`complete: true`, `failure: null`, 6,968.2 process CPU seconds, 13,237,655,034
calls and zero oracle skips. The [raw report archive](runs/WP-S1-structured-mac-913-20261130/structured-osx-arm64.tar.gz)
has SHA-256 `031640c4831d02fd475f200f4d52b1822ed040da5a8412624818f557caca2986`.

The earlier [source-573 pass](CABS_STRUCTURED_MAC_SECOND_20261129.md) contributed
8,974.4 CPU seconds. The [combined verification](runs/WP-S1-structured-mac-913-20261130/verification.json),
SHA-256 `9b75bb17af6ff417cfda452164ca77e7f32b10fab17ad99aef7d51d0d9257423`,
accepted both archives against the same 27-seed inventory and four-hour Mac
floor. Their random seeds differ. Together they earned **4.428 process CPU-hours**
and 31,557,719,826 calls, with zero failures and oracle skips.

The trust target, `SignatureTrustAnswer`, `CabInspector.TrustStatus`, its seed
generator and linked signed fixture are unchanged from source 573 through the
current branch. Source-913's [Ubuntu seal and Windows/Mac 119-input replay](CABS_TRUST_LINUX_FUZZ_913_20261130.md)
passed, as did the [4.293-hour Windows structured lane](CABS_STRUCTURED_WINDOWS_CONTINUATION_20261130.md).
The four platform and campaign components now establish `G-SIG (c)`.
`G-SIG (d)` still requires the independent implementation review before the
signature extra can pass its overall gate.
