# Current-source LZX retained-memory measurement

On 1 December 2026, the Windows x64 Release test
`CabLzxEncoderTests.Memory_is_within_the_constant` passed 1/1 at branch commit
`c244f286a260ad2efd8afd68e26edb9e118fb339`. There are no `src` or
`tests` changes between this commit and source
`4b0d34bd4eb1e735471edff90e86d4bdbf6021bc`, which built the current
six-item benchmark matrix. The test DLL SHA-256 was
`c556092c87b90322585a16552fe24f1f11992d3bf40aa2bb0b7720a484d9997b`;
the Writing DLL SHA-256 remained
`1491f47fc149bc700bdae58d10bfc020830af0f8bc4df8ae5655cb3b3b19020b`.

The [raw TRX](runs/WP-L5-current-c760-20261201/memory-current.trx)
(SHA-256 `67bc592396596cbacfa5ccd818c210301abdc3b79fc25f27e79636a0fc6420d9`)
and [console log](runs/WP-L5-current-c760-20261201/memory-current.log)
(SHA-256 `d63003360a5e2cc5ca0fba01edb67b26806970445d1b59221d618f6fb85e8a9c`)
record **83,000,436 retained array bytes** against the 83,886,080-byte
bound. The build emitted a NuGet vulnerability-data network warning; the test
run itself had zero failures. This establishes the current-source retained
array component of G-LZX-4 and G-LZX-5. Their speed, process peak and
extractor conditions still require the complete gate measurement.
