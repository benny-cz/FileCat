# Archive fixtures

These sample archives come unchanged from the test suite of SharpCompress
(https://github.com/adamhathcock/sharpcompress, `tests/TestArchives/Archives`), which is licensed under the MIT
license, Copyright (c) Adam Hathcock. They exercise FileCat's read-only archive formats (ADR-07, P8): RAR 4 and 5
(solid, encrypted, multi-volume), 7z (LZMA2, solid, encrypted members), and compressed TAR (xz, zstd). FileCat creates
its other fixtures (TAR, gzip, bzip2, ISO) in the tests themselves.

`EmptyEntries*.7z` are FileCat-owned I134 regression fixtures generated with 7-Zip 24.01. They hold
`a-empty.txt` and `folder/b-empty.txt` (zero bytes), `payload.txt` (`alpha`) and `other.bin` (`beta beta`).
Solid/non-solid variants use `-ms=on`/`-ms=off`; encrypted variants use the disposable test password
`owned-test-password`, with `-mhe=off`/`-mhe=on`. Independent technical listings and extraction verify
every input byte. They test empty-stream metadata, readable empty files and retained encryption refusal.

`Rar2.multi.rar` and `Rar2.multi.r00` through `.r05` are unchanged legacy-named RAR fixtures
from SharpCompress tag 0.50.4, commit `c083c6efd843a844b0c8f7878787360e815be781` (same MIT license above).
All seven downloaded files match the pinned upstream Git blobs. Independent 7-Zip 24.01
extraction from the primary `.rar` verifies all three member hashes used by the regression.
Its secondary-volume extraction can start without the primary and fail; it is not an oracle
for FileCat’s secondary-volume discovery policy. The complete primary extraction supplies the bytes.

`PureUdfRevisions.zip` contains six FileCat-owned 32 MiB pure UDF images, compressed for storage.
macOS’s native `newfs_udf` formats revisions 1.02, 1.50, 2.00, 2.01, 2.50 and 2.60; the native
filesystem writes known empty, ASCII, Unicode, long-name and binary files, plus an empty directory.
`PureUdfRevisions.json` pins every final image and every member, including macOS-created
`.fseventsd` files. A fresh read-only native inventory and independent 7-Zip 24.01 extraction
match complete names/directories and exact bytes. The initial writable-census timing failure is
retained in private release evidence. Images are detached, immutable and have no ISO 9660 descriptor.
ZIP SHA-256: `446727ee330fb8b80f9375691c79516339c7ae4e091dcc723fc90744ea4419eb`.

`InPlaceAlpha.7z` and `InPlaceOmega.7z` are FileCat-owned same-size rewrite controls,
generated with 7-Zip 24.01 (x64) using `a -t7z -mx=0 -mtc=off -mta=off -mtm=off`.
Each holds one 4,096-byte file, `alpha.txt` (all zero bytes) or `omega.txt`
(all `0xA7` bytes). Both archives are 4,206 bytes. Their SHA-256 digests are
`7931db9acac5fd0124f8189684fa71e10cf20b767caee3c29e282d314b88e419` and
`9ba572ab801806f6cf4151fb358c24f7a7f10cfedfa3229d5115cb1cc76efc48`, respectively.

`7Zip.PPMd.7z` comes unchanged from SharpCompress 0.50.5, commit `e4193af83b6ec8bdd5fb4f6ebffc2315dd3fc626`
(same MIT license above): fetched by its Git blob ID `d39fd63d4f02e4e4a8e96c24c11ef2a7188662de` and rehashed with
`git hash-object` to that ID (59,761 bytes, SHA-256
`8a0a027b14d9eb3cab2910525d422a1acd444d92daa05a4a27e2406be32a9b27`). It holds the same three files as the other
SharpCompress fixtures in two PPMd folders (order 6, 16 MiB of model memory; the executable's with BCJ).

`FileCat.PPMd.*.7z` are FileCat-owned 7z PPMd fixtures, and `FileCat.PPMd.json` pins them, generated with
`python -I eng/make-ppmd-fixtures.py tests/FileCat.Core.Tests/TestData/Archives` and 7-Zip 24.01 (x64). The script
generates their members itself, the same bytes on every machine: seeded text (`text.txt`, 256 KiB; `large.txt`,
768 KiB; `notes/readme.txt`), binary records (`data/records.bin`, 96 KiB) and an empty `empty.txt`. 7-Zip packs
them with `a -t7z -m0=PPMd:o=ORDER:mem=MEMORY -ms=off|on -mtc=off -mta=off -mtm=off -mhc=on`:

- `FileCat.PPMd.o2.m64k.7z`: order 2 in 64 KiB, the least model memory 7-Zip writes (`text.txt`, four times as
  large, restarts the model);
- `FileCat.PPMd.o16.m1m.7z`: order 16 in 1 MiB, two members, each its own folder;
- `FileCat.PPMd.o32.m4m.7z`: order 32, the highest 7-Zip writes, in 4 MiB (7-Zip lowers a larger memory to
  sixteen times its input, so the archive records 4 MiB);
- `FileCat.PPMd.solid.7z`: order 8 in 8 MiB, solid (`-ms=on`): four members in one folder, the empty one included;
- `FileCat.PPMd.restarts.7z`: order 6 in 256 KiB, one member (`large.txt`) three times the model memory, which
  restarts the model 51 times.

The script then extracts every PPMd fixture (these and `7Zip.PPMd.7z`) with 7-Zip into a new folder and records
each archive's SHA-256, 7-Zip's coder listing and every extracted member's size and SHA-256 in `FileCat.PPMd.json`.
`SevenZipPpmdTests` requires FileCat's archive path and upstream SharpCompress to read exactly those members, and
extracts with 7-Zip again where it is installed. The fixtures are not reproducible byte for byte with other 7-Zip
versions; their pins are what the tests check.

`FileCat.Methods.*.7z` are FileCat-owned 7z fixtures, one per coder, for the member CRC-32 check
(`SevenZipCrcTests`). Each holds the same three members, made by a short script: `alpha.txt` (11,120 bytes:
160 numbered lines of thirteen recurring words), `beta.bin` (3,072 bytes from a linear congruential generator,
seed `0x2545F491`, multiplier 1103515245, increment 12345, taking bits 16–23) and `gamma.txt` (10,260 bytes:
"FileCat checks every member's CRC-32." 270 times). 7-Zip 24.01 (x64) packed them with
`a -t7z -m0=METHOD -ms=off -mtc=off -mta=off -mtm=off` (LZMA with `-ms=on`, so one solid folder):

| File | Coder | Bytes | SHA-256 |
|---|---|---:|---|
| `FileCat.Methods.LZMA.7z` | LZMA:24k | 3,811 | `895edf5ef9b7cb78b3463617df8c928dff6959c67dd29c314038d1f9daf58a2d` |
| `FileCat.Methods.BZip2.7z` | BZip2 | 4,414 | `f5a032a09f989725271dfc5109462a9fdc86b1cd590ee9b60e07bc2b5b7a7de2` |
| `FileCat.Methods.Deflate.7z` | Deflate | 4,093 | `b38bfbeb4cb134e9ab6915bf5424e3ce22c65f46a7120f2588fd6613470e0fd2` |
| `FileCat.Methods.Deflate64.7z` | Deflate64 (FileCat does not read it: refused as unsupported) | 4,117 | `7255f8a5efbc4acd597a6833e25583641b930475991eb9326fa9e91765276b4b` |
| `FileCat.Methods.Copy.7z` | Copy | 24,619 | `a12c63e392e9845dfbff0bd537e455a0325be91c5ae240b3ba7a3071f1b24da3` |

`FileCat.SolidPartial.7z`, `FileCat.SolidBomb.LZMA2.7z`, `FileCat.TwoFolders.BZip2.7z`, `FileCat.Bomb.tar.bz2` and
`FileCat.Bomb.tar.zst` are FileCat-owned fixtures for what a reader decodes to get past members nobody asked for
(`ArchivePassBudgetTests`). Each holds a first member and then a small `b-small.txt` (`hello from b` and a line
feed; `hello` and a line feed in the TAR). The first member is `a-lines.txt`, 975,000 bytes: 25,000 lines
"FileCat solid 7z member a, line NNNNNN", SHA-256 `b846b41e3f2e74acfb23c72948bef77d975c0a83ae355f9e2a058ba699cd92c3`.
In the others it is `a-zeros.bin`, a run of zero bytes. 7-Zip 24.01 (x64) packed the 7z files with
`-mtc=off -mta=off -mtm=off`; GNU tar 1.35 and bzip2 1.0.8 (in Git for Windows) made the TAR:

| File | Made with | First member | Bytes | SHA-256 |
|---|---|---|---:|---|
| `FileCat.SolidPartial.7z` | `a -t7z -ms=on -mx=5`: one solid folder | `a-lines.txt` | 2,343 | `48529bf146f891d586b93fee81f7d17512d26a7f4ab16fae259aa1f2fb05d546` |
| `FileCat.SolidBomb.LZMA2.7z` | `a -t7z -ms=64g -m0=LZMA2 -mx=9`: one solid folder | 512 MiB of zeros | 78,496 | `e4ef3c3ec0198cd5de58c486d88ead58fb7162f229e7f58226481c8537cb32b9` |
| `FileCat.TwoFolders.BZip2.7z` | `a -t7z -ms=on -m0=BZip2 -mx=9`: 7-Zip gives each member its own folder | 512 MiB of zeros | 632 | `22b13a1aff5fba9bce78b43d0cddc51c6e847c2456b6350b064330ad653ba12a` |
| `FileCat.Bomb.tar.bz2` | `tar -cf - a-zeros.bin b-small.txt \| bzip2 -9` | 2 GiB of zeros | 1,710 | `5f3569ce3065bc79609649f0c8a527efa2adf6b04c95356501e7ceb887b23756` |
| `FileCat.Bomb.tar.zst` | `eng/make-tar-zst-bomb.py`: the same TAR as one zstd frame, the zeros as RLE blocks | 2 GiB of zeros | 73,740 | `f978d070d40814be403405d668065493f225bf51ec9cb919f165391360665f62` |

Both TAR fixtures hold the same TAR stream, SHA-256 `a2cbef803ebfb8bedc0b6f3d10baa22fe33a1d90c7437e872e82a13563b8b496`.
zstd decodes it at memory speed, so the tests that read a gigabyte of it to reach the expansion limit stay fast on a
slow runner; the cancellation test keeps bzip2, which is slow enough to be canceled inside the member.

The other `Rar*` fixtures (RAR 1.5 through 5, stored, solid, multi-volume under both naming
schemes, comments, BLAKE2sp hashes, encrypted members and headers, and the damaged
`Rar.malformed_512byte.rar` and `Rar.issue1050.rar`) come unchanged from SharpCompress 0.50.5,
commit `e4193af83b6ec8bdd5fb4f6ebffc2315dd3fc626` (same MIT license above). Each was fetched by
its Git blob ID and rehashed with `git hash-object` to that ID. They are the differential corpus of
FileCat's own RAR reader (`RarReaderTests`) against the retired SharpCompress RAR path.

`libarchive/` holds libarchive's RAR test corpus, unchanged in content: every
`libarchive/test/test_read_format_rar*.rar.uu` of libarchive v3.8.1 (tag object `7118f97c26bf0b2f426728b482f86508efc81d02`),
fetched by Git blob ID, rehashed to that ID and uudecoded (BSD 2-Clause, Copyright (c) 2003-2007 Tim Kientzle,
2011 Andres Mejia, 2018 Grzegorz Antoniak and libarchive contributors). It adds real RAR-made archives that the
SharpCompress set lacks (RAR 3 PPMd/LZSS switching, the RAR 3 filters, compression levels, RAR 5 ARM filter,
multi-volume sets) and the damaged files that once crashed real decoders (`RarLibarchiveCorpusTests`).

## FileCat cabinet fixtures

`FileCat.Cab.*.cab` and `FileCat.CabSet.*.cab` are FileCat-owned fixtures. The inputs come from
`CabFixtureInputs.cs`; `eng/validation/cab-archive/CabInterop make-fixtures` packed the 28 committed cabinets on
Windows 10.0.26320.10022 with `makecab.exe` 5.00 (SHA-256
`0580e09a7c12f3144fcef1eea64067b5ba36a2070d31db01b697cac1ca64d369`) and `cabinet.dll` 5.00 (SHA-256
`5a40a149fa96a2788ba281e2e964ac983de3c6ea931e9df44b6693f1fae10edf`). Windows `expand.exe` and
`extrac32.exe` extracted their expected members. `FileCat.Cab.json` pins each cabinet's bytes and structure, each
input, each member, and the reference tools. The native cabinet timestamps depend on the build machine's time zone;
the pinned hashes identify these exact test files.

`CabFragments/{Stored,Mszip,Lzx}/p1.cab` through `p5.cab` are FileCat-owned small-media sets made with the pinned
`makecab.exe` and `cabinet.dll` from the 75,000-byte seeded input in `eng/validation/cab-archive/make_small_media_fixtures.py`.
`FileCat.Cab.Fragments.json` pins all 15 parts, their CAB fields, and the input hash. The generator reproduced all
15 hashes in two independent scratch directories.

`FileCat.Cab.Installer.msi` is a Windows Installer database made by `CabInterop make-msi` through
`WindowsInstaller.Installer` on the same Windows build. It contains exactly `_Tables`, `_Columns`, `_StringPool`,
`_StringData`, `Media`, `File`, and `sample.cab`; the `Media` table names its embedded stream and the neighbouring
`FCEXT1.CAB`. The CAB payloads came from the FileCat test builder and contain no vendor code. After Commit, the
generator clears the root storage's creation and modification FILETIME fields, which are irrelevant to reading this
fixture; two independent runs then gave identical hashes. Windows Installer reopened the normalized database and
returned the two expected `Media.Cabinet` values. `FileCat.Cab.json` records the seven-stream inventory, the
normalization, `msi.dll` 5.0.26100.10021 (SHA-256
`35608abf26fb5d74ae2f1911c8894aa3a872c0a7fefa2d4b4b319c48b095c905`), and these pins:

| File | Bytes | SHA-256 |
|---|---:|---|
| `FileCat.Cab.Installer.msi` | 20,480 | `7c6edb23957b4703bc23481d1da52040bcf40d4d793303d7f5d544e78ebc42e2` |
| `FCEXT1.CAB` | 116 | `83f361fc183a2539284ca1ad997dbdec0306274f898b7f67aa27e44329c7fef1` |

`FileCat.ZipPassword.*.zip` are FileCat-owned password-protected ZIP fixtures generated with 7-Zip 24.01 (x64) on
2026-12-07, with the disposable test password `filecat-test`. Each holds `hello.txt` (37 bytes, "Hello from a
password-protected ZIP." and a line feed, SHA-256 `7c30f1180ddd83bbce18833cb198f5420c227bc76f050c6f3052759dc6dff103`)
and `pattern.bin` (700 bytes, byte *i* = (7*i* + 3) mod 251, SHA-256
`9faad7a877054fb8bb500e15e8a1d3cff65778822c22be9fa48eeb31b8464cba`), added from their folder with
`7z a -tzip -pfilecat-test`: `-mem=ZipCrypto -mx=5` (Deflate), `-mem=ZipCrypto -mx=0` (stored),
`-mem=AES128 -mx=0`, `-mem=AES192 -mx=5` and `-mem=AES256 -mx=5` (WinZip AES, AE-2). `Stream` was written to standard
output (`-mem=ZipCrypto -mx=5 -so`), so its members carry data descriptors (general-purpose bit 3), the layout whose
ZipCrypto check byte may be the modification time's. `7z t -pfilecat-test` reports every one intact.

| File | Bytes | SHA-256 |
|---|---:|---|
| `FileCat.ZipPassword.ZipCrypto.Deflate.zip` | 635 | `91459397a9c5686eab18902552a8e8a237d8a08e4d42baa2f4e3928b2919a51f` |
| `FileCat.ZipPassword.ZipCrypto.Stored.zip` | 1,047 | `611ca0a28616aaa8be230ff55d4578fbd8d5f56e20ed9823a50bfeb450db0a45` |
| `FileCat.ZipPassword.ZipCrypto.Stream.zip` | 672 | `c2c2f3b2d74673e07d95cbc4dbb25a6a0632afdd2db7f632ad367c265b19125a` |
| `FileCat.ZipPassword.Aes128.Stored.zip` | 1,107 | `c89a9c75e2dc3aae0779de4daa60e291f9ecc6e509d8c348504cf19d4dda7c6f` |
| `FileCat.ZipPassword.Aes192.Deflate.zip` | 703 | `4c7d435a6ad324f3c456fc169eca79e58e8809b6a5b7d4d6f895d47d910e9e44` |
| `FileCat.ZipPassword.Aes256.Deflate.zip` | 711 | `bd2713d49836bb0019ea4591e0d114a00bdb1647c3e76d49330ea7f834aebaea` |
