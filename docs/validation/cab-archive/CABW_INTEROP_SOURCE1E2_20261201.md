# CAB writer matrix W on source 1e2

Matrix W passed again on source commit
`1e2ee6931d7314a8bdc4a80a62b36a68013a2b4c`, tree
`a73f7269bf7589ee0211d42f5fa18e6affd3ca91`. The three machines
hash-checked source packet
`d26c25a0a80aafc4bf64be0682748821e150df74871dbf707e512fb05b24deb0`
before using their Release `FileCat.CabInterop` builds. The later branch
commits changed fuzz harness inputs and validation evidence, but no product,
matrix or fixture input.

| Run | Cabinets passed | Retained report SHA-256 |
|---|---:|---|
| Windows writer | 43/43 | [report](runs/WP-W10-interop-1e2/windows-write.json) `22a940b198dfea8eec4e26c8e43e322683462179d961a478b67cbf3c3f697042` |
| macOS arm64 writer | 43/43 | [report](runs/WP-W10-interop-1e2/macos-write.json) `dbf291e330dcec54e7407703b07855b383b30072e555b5a0cec7cf1caa502ab8` |
| Ubuntu x64 writer | 43/43 | [report](runs/WP-W10-interop-1e2/linux-write.json) `704fdd7a0ccc6648042d9afa955ccd3800201edec0f25d04cf82d3fccb716f5d` |
| Windows extracts macOS cabinets | 41/41 | [report](runs/WP-W10-interop-1e2/windows-cross-macos.json) `eea0a9b21ccce5a13dc571794ca948dea529f8fc0e95d9c456b763ccfc0610f8` |
| Windows extracts Ubuntu cabinets | 41/41 | [report](runs/WP-W10-interop-1e2/windows-cross-linux.json) `0edea508a0b2181f030e2d9c2a64686f55724c965d29293abb547503d58597b7` |

The [comparison receipt](runs/WP-W10-interop-1e2/cabw-interop.json), SHA-256
`dc0383b8fda6f4d985b4f3581d35bf7c93d25781627875dd3a8d1df1861a9363`,
rechecked the five retained reports, all 129 writer comparison rows, and both
sets of 41 cross-extractions. Its result is `passed`; every required extraction
cell passed or matched a named expected difference. Windows extracted both
W-18 boundary cabinets with all five extractors.

The macOS transfer held 41 CABs and 308 expected member files. The CAB archive
SHA-256 was
`8d3b3be2234a6475457dd67d067c00accc0ff536ba4b6184a651f70250408016`;
its expected-member archive SHA-256 was
`cff975deffc782c1201d57782bb628428ba8e1db3364e1619beb009da92eb4c0`.
The corresponding Ubuntu archives were
`1d6d187e1f4930862be988b49b40571a7ae72784fcf5408cf8c5d445cd00c2a6`
and `39ad2afcb8662f9f1eb7ffa9949e8bb8576dee4fc7bc1e088722e285bbf1c164`.
The host verifier compared every transferred CAB and expected member's length
and SHA-256 to its writer report before extraction. Transfer archives and the
large W-18 outputs remain in ignored local storage.

The Windows first attempt selected its system bsdtar 3.8.9 and reported an
LZX decompression error on W-04. The final Windows writer and cross runs used
the pinned bsdtar 3.8.11 binary, SHA-256
`c94142e5f02024d5ca65cb6f7eebc6be8e609be1ff1b6152c50f45e89fc50a46`,
which passed W-04 and every other required cell. The retained reports replace
only host or absolute checkout identifiers; cabinet results, member hashes and
extractor outcomes match the original reports. The raw report SHA-256 values,
in table order, were
`c86f4440ce42400ab5eb003093dbb0589766f968e7e383728479360ca9c43214`,
`02b180374fc1a2c6073f7a24b65571fc0b4e838d40b53bef0febce0334ac91bb`,
`e4487e89af121f6171ff7074a635eb2c47fd07ee5a5177cbbba65e7bf4c26f1f`,
`57edb4ebee93a4a36602991c55ad80f4e5e0bb2a21c99309f5705802ef54d47f`,
and `cc0a8a7eba4f371f6eec9ef9a6db39d1ed539654533d7d29bc611ab4b97059d2`.
