# LZX first-tuple current-source qualification, run 1

The frozen six-item corpus was measured with the first `CODECS.md` §5.10 tuple `(4,16,32; Normal 48/2; Best 1024/4)` against the pinned Windows `makecab`. The source checkout was commit `105280f58fc93d79ec5e4a48d7849a4ce9be22e5`, tree `5312b554aa85212b194d0d9103064c0713800165`, from the source packet with SHA-256 `b93953445d487118d996207ad3fe311b8b4e5445e8f6ffd3e862112c11e9b8ed`. The corpus record SHA-256 was `91c91ca53f0062d6472dc0a41b3998caf52331e9cb218ab8bd383cc9c728fdd0`. The benchmark DLL had SHA-256 `4c59d42af473c05980d68f49829456c2cb1a01e704379722420f013ac9a85248` and its `FileCat.Archives.Writing.dll` had SHA-256 `7e8c221651f3f8518bde2c3bb61646d481d7234d53661bf6630414ee74ae6a1f`. Both were copied from a later branch build after `git diff 105280f58..c41578dd -- src/FileCat.Core src/FileCat.Archives eng/validation/cab-archive/CabLzxBenchmark` returned no differences.

The [gate receipt](runs/WP-L5-first-tuple-105-run1/gates.json), SHA-256 `34290879476d7a115f3945823f80f3647fc2ad86f18749df1d22d7207d789c41`, checked all [28 size reports](runs/WP-L5-first-tuple-105-run1/size), six [speed reports](runs/WP-L5-first-tuple-105-run1/speed), eight [synthetic reports](runs/WP-L5-first-tuple-105-run1/synthetic), extractor receipts and the [memory test TRX](runs/WP-L5-first-tuple-105-run1/memory-105.trx), SHA-256 `1f47bc36ef7cb5498272523b7db4d1f5297dc427c9d2b65598451602c586ef09`. All 98 generated cabinets are retained in the local packet at `{repo}\.tmp\cab-lzx-first-tuple-105-packet.tar`, SHA-256 `2e4aa42cd6dd16b6d8a7e8776048d822ef941acd457791660f80e0765c94e11b`.

| Condition | Result | Measurement |
|---|---|---|
| G-LZX-1, Best solid size | Passed | Maximum FileCat/reference payload ratio over windows 15–21: 0.99713954. |
| G-LZX-2, Best per-file size | Passed | Maximum sum ratio: 0.99643861. |
| G-LZX-3, extraction | Passed | [Windows receipt](runs/WP-L5-first-tuple-105-run1/windows-extractors.json), SHA-256 `1a27f54fdc9ac32d2495b13e4b7d59d70fed0522549a6ad62c2f43df0922a07d`: 392/392 Expand, Extract32, Explorer and 7-Zip cells. [Ubuntu receipt](runs/WP-L5-first-tuple-105-run1/ubuntu-bsdtar.json), SHA-256 `25bc2aeee5724ac8fdd578ed47077943d18e7e805cff17b1be4a79a34cb808df`: 98/98 `bsdtar` 3.7.2 cells. All extracted lengths and SHA-256 values matched the corpus. Windows' bundled `bsdtar` 3.8.9 was excluded from this script because its W-04 regression is separately documented in the writer matrix; the LZX gate's Linux `bsdtar` requirement passed. |
| G-LZX-4, Best speed and memory | Passed | Window-21 solid: 52.984375 processor seconds, 1.4544 s/MiB against the 2 s/MiB limit. Worst single-input rate: 2.21 s/MiB against 3. Retained arrays: 83,000,436 bytes against 83,886,080; maximum working set: 130,826,240 bytes against 192 MiB. |
| G-LZX-5, Normal speed and memory | Open | Solid payload maximum ratio: 1.00091784 against 1.05; worst single-input rate: 1.12 s/MiB against 1.5; memory passed. Window-21 solid used 27.078125 processor seconds, 0.74328 s/MiB against the 0.5 s/MiB limit, so the receipt reports `false`. |

The Windows solid-speed run overlapped long Ubuntu VM fuzz campaigns. That overlap may have affected processor time; this run alone does not establish the cause. The earlier first-tuple measurement on a different source recorded 16.203125 processor seconds for the same Normal solid case. Repeat the exact current-source Normal speed measurement when the host is quiet, retain both runs, and keep G-LZX-5 and WP-L5 open until a qualifying run exists. The three-platform current-source determinism record is [separate](LZX_DETERMINISM_CURRENT_20261130.md).

## Normal solid speed repeat under ongoing VM load

A second run on 30 November used the same frozen six-item corpus, benchmark DLL
SHA-256 `4c59d42af473c05980d68f49829456c2cb1a01e704379722420f013ac9a85248`
and Writing DLL SHA-256
`7e8c221651f3f8518bde2c3bb61646d481d7234d53661bf6630414ee74ae6a1f`,
with fresh output. The [raw report](runs/WP-L5-first-tuple-105-run2/speed/w21-l2-solid/report.json)
has SHA-256 `1b6258da49f555c9f9ac82150e5fa428d08079adc0f98a488950b6f1e1a991e3`.
The 38,200,048-byte corpus took **28.65625 processor seconds**, or
**0.78660 s/MiB**, against the **0.5 s/MiB** limit. The payload and cabinet
lengths matched run 1; the generated FileCat cabinet has SHA-256
`0068365694cb63efa5a4ae52f5667b512af7283b17e1eac26515669c3161b448`
and remains in the local fresh-output directory. The Linux VM fuzz and Windows
trust mutation runs were still active. This repeat also fails G-LZX-5; a
controlled quiet run is still required before attributing the speed gap to
the encoder or the host load.

## Third Normal solid run under active validation load

A fresh Windows run with the same six frozen inputs, benchmark DLL SHA-256
`4c59d42af473c05980d68f49829456c2cb1a01e704379722420f013ac9a85248`
and Writing DLL SHA-256
`7e8c221651f3f8518bde2c3bb61646d481d7234d53661bf6630414ee74ae6a1f`
completed on 30 November. The [raw report](runs/WP-L5-first-tuple-105-run3/speed/w21-l2-solid/report.json),
SHA-256 `5358ee5ad9190159b022f701345e0fab40db51422a6cd033e9e0f7db6d3c297e`,
records **32.484375 processor seconds**, or **0.89168 s/MiB**, against the
**0.5 s/MiB** limit. The payload and cabinet lengths matched runs 1 and 2.
Windows full suites, Windows trust mutation and Ubuntu VM fuzz were active.
This is a third nonpassing run under load; it does not decide G-LZX-5. The
generated cabinet remains in the local output folder
`{repo}\.tmp\cab-lzx-first-tuple-105-speed-repeat3`.

## Match-finder test refactor probe under active validation load

The first tuple at source commit `535a8957e7d89854d4fe4667b03e0ec75a425e46`
was measured for the Normal, window-21 solid corpus after extracting match-cache
normalization for direct tests. The [raw report](runs/WP-L5-first-tuple-535-probe/report.json),
SHA-256 `4638681fcf82e1287d9d389b9bda7d71a282bafffbb0451c42898fd50d221812`,
records 30.515625 processor seconds, or 0.83764 s/MiB. The benchmark DLL was
`e3a6283bbc87ea22189d053d549e0cc23e3b8ca75cad759365b1da43d2e9bc52`
and its Writing DLL was
`20558e572761c75373f814008185bd42f8330ef6813f80e339c294df2c5a721f`.
The output cabinet SHA-256 remained
`0068365694cb63efa5a4ae52f5667b512af7283b17e1eac26515669c3161b448`,
matching the earlier source's payload and cabinet lengths. Windows trust mutation
and Ubuntu VM fuzz were active. This probe does not pass G-LZX-5; a quiet-host
current-source run is still required.

## Gate status after the encoder change

Commit `535a8957e7d89854d4fe4667b03e0ec75a425e46` changed
`CabLzxEncoder.PackageMerge` and `CabLzxMatchFinder` after the source-105
first-tuple gate receipts. The three-platform source-535 determinism check
matched its pinned payload hashes, but it does not repeat the complete size,
extractor, speed and memory gate measurements. The implementation plan's
§7.5 therefore leaves G-LZX-1 through G-LZX-4 Planned on the present branch;
G-LZX-5 was already open. The source-105 receipts remain valid historical
measurements, and all five gates need current-source qualification before
WP-L5 can pass.
