# LZX source control under the same Windows load

The current LZX encoder and the earlier source-105 encoder ran the same frozen
six-item window-21 Normal solid benchmark back to back on the Windows x64 test
machine on 1 December 2026. The current benchmark DLL SHA-256 was
`bddec4460249f44be527d6afcef7689c9a52cbb904520f494c10a54e23257b9f`
and its Writing DLL SHA-256 was
`1491f47fc149bc700bdae58d10bfc020830af0f8bc4df8ae5655cb3b3b19020b`.
The source-105 benchmark DLL SHA-256 was
`4c59d42af473c05980d68f49829456c2cb1a01e704379722420f013ac9a85248`
and its Writing DLL SHA-256 was
`7e8c221651f3f8518bde2c3bb61646d481d7234d53661bf6630414ee74ae6a1f`.
Both used corpus record SHA-256
`91c91ca53f0062d6472dc0a41b3998caf52331e9cb218ab8bd383cc9c728fdd0`.

| Run | Source commit | Processor seconds | Seconds/MiB |
|---|---|---:|---:|
| [Current before](runs/WP-L5-current-c760-20261201/speed-control/current-before.json) | `4b0d34bd4eb1e735471edff90e86d4bdbf6021bc` | 44.015625 | 1.20821 |
| [Source-105 control](runs/WP-L5-current-c760-20261201/speed-control/source105.json) | `105280f58fc93d79ec5e4a48d7849a4ce9be22e5` | 42.984375 | 1.17990 |
| [Current after](runs/WP-L5-current-c760-20261201/speed-control/current-after.json) | `4b0d34bd4eb1e735471edff90e86d4bdbf6021bc` | 44.4375 | 1.21979 |

The [report-hash manifest](runs/WP-L5-current-c760-20261201/speed-control/report-hashes.json)
has SHA-256 `ddee350f2004b009a26260cb62e86344aec714533cc49f002d5fa1467a599360`.
All three reports recorded the same payload and the cabinet SHA-256
`0068365694cb63efa5a4ae52f5667b512af7283b17e1eac26515669c3161b448`.
The source-105 control's 1.17990 s/MiB under this host load is also above the
0.5 s/MiB Normal solid limit; source 105 used 0.74328 s/MiB in its earlier
loaded gate run. The two source versions' similar times here do not identify a
code regression in the later test refactor. The Ubuntu VMware campaign and
Windows fuzz lanes were active for this control. A controlled quiet-host run
is still needed before the production encoder or gate status is changed.
